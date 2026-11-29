using System.Numerics;
using HousecarlCore;
using Xunit;
using V = SkyWright.Engine.LightScene.Vector3D;

namespace SkyWright.Engine.Tests;

public sealed class LightInstanceTests
{
    static TriangleSoup Plane(float x = 0, bool reverse = false) => new(
        new[] { new Vector3(x, -2, -2), new Vector3(x, 2, -2), new Vector3(x, 0, 2) },
        reverse ? new[] { 0, 2, 1 } : new[] { 0, 1, 2 });

    static void EqualFacing(FacingResult expected, FacingResult actual)
    {
        Assert.Equal(expected.Rays, actual.Rays);
        Assert.Equal(expected.Front, actual.Front);
        Assert.Equal(expected.Back, actual.Back);
        Assert.Equal(expected.None, actual.None);
        Assert.Equal(expected.BackByOwner.OrderBy(x => x.Key), actual.BackByOwner.OrderBy(x => x.Key));
    }

    [Fact]
    public void LI1_triangle_indexes_are_built_only_for_reached_objects()
    {
        var work = new LightSceneWork();
        var parts = Enumerable.Range(0, 20).Select(i => (Plane(i * 100), (string[]?)null, i)).ToArray();
        var scene = new LightInstanceScene(parts, work);
        Assert.Equal(0, work.InstanceIndexesBuilt);
        Assert.Equal(0, work.WholeSceneFallbacks);
        EqualFacing(new LightScene(parts).Facing(new(-1, 0, 0), 10, 1), scene.Facing(new(-1, 0, 0), 10, 1));
        Assert.Equal(1, work.InstanceIndexesBuilt);
        Assert.Equal(0, work.WholeSceneFallbacks);
    }

    [Fact]
    public void LI2_transformed_opaque_alpha_degenerate_and_empty_scenes_keep_all_facing_counts_and_owners()
    {
        foreach (float scale in new[] { .1f, 1f, 2f, -1f })
        foreach (float angle in new[] { 0f, .73f })
        foreach (var at in new[] { new Vector3(-3, 0, 2), new Vector3(5, 1, 1), Vector3.Zero })
        foreach (double radius in new[] { .5, 2, 8, 20, 80 })
        {
            var rotation = Quaternion.CreateFromYawPitchRoll(angle, angle / 2, angle / 3);
            TriangleSoup Place(TriangleSoup s) => new(s.Vertices.Select(v => Vector3.Transform(v, rotation) * scale + new Vector3(2, 1, 0)).ToArray(), s.Indices);
            var parts = new[] {
                (Place(Plane()), (string[]?)null, 2), (Place(Plane(5, true)), (string[]?)null, 17),
                (Plane(-1), new[] { "alpha" }, 99),
                (new TriangleSoup(new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitX * 2 }, new[] { 0, 1, 2 }), (string[]?)null, 100),
            };
            EqualFacing(new LightScene(parts).Facing(at, radius), new LightInstanceScene(parts).Facing(at, radius));
        }
        EqualFacing(new LightScene(Array.Empty<(TriangleSoup, string[]?, int)>()).Facing(Vector3.Zero, 10),
            new LightInstanceScene(Array.Empty<(TriangleSoup, string[]?, int)>()).Facing(Vector3.Zero, 10));
    }

    [Fact]
    public void LI3_detailed_areas_keep_the_original_whole_scene_accumulation_and_owner_maps()
    {
        var parts = new[] { (Plane(), (string[]?)null, 17), (Plane(5, true), (string[]?)null, 9) };
        var work = new LightSceneWork();
        var instance = new LightInstanceScene(parts, work);
        var expected = new LightScene(parts).Leak(new(2, 0, 0), 20, 1);
        var actual = instance.Leak(new(2, 0, 0), 20, 1);
        Assert.True(expected.Lit > 0);
        Assert.Equal(expected.Lit, actual.Lit);
        Assert.Equal(expected.Leak, actual.Leak);
        Assert.Equal(expected.Samples, actual.Samples);
        Assert.Equal(expected.ReceiverTriangles, actual.ReceiverTriangles);
        Assert.Equal(expected.LitByOwner.OrderBy(x => x.Key), actual.LitByOwner.OrderBy(x => x.Key));
        Assert.Equal(expected.LeakByOwner.OrderBy(x => x.Key), actual.LeakByOwner.OrderBy(x => x.Key));
        Assert.Equal(1, work.WholeSceneFallbacks);
        Assert.Equal(0, work.InstanceIndexesBuilt);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LI4_coincident_back_owners_or_opposing_faces_keep_the_original_tie_result(bool reversed)
    {
        // Six triangles share one original leaf but split into two instance leaves: without fallback,
        // the two traversal orders end at different owners (and different facing when reversed).
        var parts = Enumerable.Range(0, 6).Select(i => (Plane(reverse: reversed && i >= 3), (string[]?)null, 17 + i)).ToArray();
        var work = new LightSceneWork();
        var instance = new LightInstanceScene(parts, work);
        EqualFacing(new LightScene(parts).Facing(new(-1, 0, 0), 10, 1), instance.Facing(new(-1, 0, 0), 10, 1));
        Assert.Equal(1, work.AmbiguousRays);
        Assert.Equal(1, work.WholeSceneFallbacks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LI5_tolerated_triangle_edges_keep_original_group_dependent_pruning(bool widerGroup)
    {
        var triangle = new TriangleSoup(new[] { Vector3.Zero, new Vector3(0, 1_000_000, 0), new Vector3(0, 0, 1_000_000) }, new[] { 0, 1, 2 });
        var parts = new List<(TriangleSoup, string[]?, int)> { (triangle, null, 1) };
        if (widerGroup) parts.Add((new TriangleSoup(new[] { new Vector3(100, -10, 0), new Vector3(100, -8, 0), new Vector3(100, -10, 2) }, new[] { 0, 1, 2 }), null, 2));
        var origin = new V(-1, -.0001, 1);
        var direction = new V(1, 0, 0);
        var expected = new LightScene(parts).Ray(origin, direction, 10);
        var work = new LightSceneWork();
        var actual = new LightInstanceScene(parts, work).Ray(origin, direction, 10);
        Assert.Equal(expected, actual);
        Assert.Equal(widerGroup, actual is not null);
        Assert.Equal(1, work.WholeSceneFallbacks);
    }

    [Fact]
    public void LI6_receiver_presence_and_cancellation_keep_the_shared_sampler_contract()
    {
        var parts = new[] { (Plane(), (string[]?)null, 17), (Plane(5, true), (string[]?)null, 9) };
        foreach (double radius in new[] { 0d, 1d, 20d, double.NaN })
        {
            var work = new LightSceneWork();
            var instance = new LightInstanceScene(parts, work);
            var expected = new LightScene(parts).ReceiverPresence(new(2, 0, 0), radius);
            var actual = instance.ReceiverPresence(new(2, 0, 0), radius);
            Assert.Equal(expected.Present, actual.Present);
            Assert.Equal(expected.LegacyAreas is null, actual.LegacyAreas is null);
            Assert.Equal(1, work.WholeSceneFallbacks);
        }
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var cancelledWork = new LightSceneWork();
        var cancelled = new LightInstanceScene(parts, cancelledWork);
        Assert.Throws<OperationCanceledException>(() => cancelled.ReceiverPresence(Vector3.Zero, 10, cancellationToken: cancel.Token));
        Assert.Equal(0, cancelledWork.WholeSceneFallbacks);
    }

    [Fact]
    public void LI7_malformed_unvisited_geometry_cannot_disappear_as_clean()
    {
        var bad = new TriangleSoup(new[] { new Vector3(10000, 0, 0) }, new[] { 0, 1, 2 });
        Assert.Throws<ArgumentException>(() => new LightInstanceScene(new[] { (bad, (string[]?)null, 1) }));
        var nonOpaque = new[] { (bad, (string[]?)new[] { "alpha" }, 1) };
        EqualFacing(new LightScene(nonOpaque).Facing(Vector3.Zero, 20), new LightInstanceScene(nonOpaque).Facing(Vector3.Zero, 20));
    }

    [Fact]
    public void LI8_multi_level_instance_and_triangle_trees_match_the_original_on_seeded_clouds()
    {
        var random = new Random(271828);
        float Draw(float extent) => (float)(random.NextDouble() * 2 - 1) * extent;
        Vector3 Point(float extent) => new(Draw(extent), Draw(extent), Draw(extent));
        for (int corpus = 0; corpus < 12; corpus++)
        {
            float scale = corpus % 3 == 0 ? 1 : corpus % 3 == 1 ? 1000 : 1_000_000;
            var parts = new List<(TriangleSoup, string[]?, int)>();
            for (int owner = 0; owner < 24; owner++)
            {
                var center = Point(30) * scale;
                var vertices = Enumerable.Range(0, 72).Select(_ => center + Point(8) * scale).ToArray();
                var tags = Enumerable.Range(0, 24).Select(i => i % 7 == 0 ? "alpha" : "opaque").ToArray();
                parts.Add((new(vertices, Enumerable.Range(0, 72).ToArray()), tags, owner));
            }
            var original = new LightScene(parts);
            for (int position = 0; position < 12; position++)
            {
                var at = Point(40) * scale;
                var radius = (5 + random.NextDouble() * 90) * scale;
                EqualFacing(original.Facing(at, radius), new LightInstanceScene(parts).Facing(at, radius));
            }
        }
    }
}
