using System.Numerics;
using HousecarlCore;
using Xunit;

namespace SkyWright.Engine.Tests;

public class LightReceiverTests
{
    static TriangleSoup Plane(float z = 0, bool reverse = false) => new(
        new[] { new Vector3(-16, -16, z), new Vector3(16, -16, z), new Vector3(0, 32, z) },
        reverse ? new[] { 0, 2, 1 } : new[] { 0, 1, 2 });

    static LightScene Scene(TriangleSoup soup, string[]? tags = null) => new(new[] { (soup, tags, 1) });

    [Fact]
    public void LR1_receiver_present_matches_full_lit_and_leaked_sum()
    {
        var scene = Scene(Plane());
        var at = new Vector3(0, 0, 10);
        var full = scene.Leak(at, 80);
        Assert.True(full.Lit > 0);
        Assert.True(scene.HasReceiver(at, 80));
    }

    [Fact]
    public void LR2_blocked_back_facing_occluder_does_not_remove_receiver()
    {
        var scene = new LightScene(new[] { (Plane(), (string[]?)null, 1), (Plane(5, reverse: true), (string[]?)null, 2) });
        var at = new Vector3(0, 0, 10);
        var full = scene.Leak(at, 80);
        Assert.Equal(0, full.Lit);
        Assert.True(full.Leak > 0);
        Assert.True(scene.HasReceiver(at, 80));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    public void LR3_out_of_reach_has_no_receiver(double radius)
    {
        var scene = Scene(Plane());
        Assert.False(scene.HasReceiver(new Vector3(0, 0, 10), radius));
    }

    [Fact]
    public void LR4_back_faces_and_nonopaque_surfaces_are_not_receivers()
    {
        var at = new Vector3(0, 0, 10);
        Assert.False(Scene(Plane(reverse: true)).HasReceiver(at, 80));
        Assert.False(Scene(Plane(), new[] { "alpha" }).HasReceiver(at, 80));
        Assert.False(new LightScene(Array.Empty<(TriangleSoup, string[]?, int)>()).HasReceiver(at, 80));
    }

    [Fact]
    public void LR5_sampling_positions_not_continuous_triangle_distance_decide()
    {
        // One subtriangle, centroid (1/3,1/3,0). The light is near a vertex,
        // but the one sample lies outside its radius.
        var triangle = new TriangleSoup(new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }, new[] { 0, 1, 2 });
        var scene = Scene(triangle);
        Assert.False(scene.HasReceiver(new Vector3(0, 0, 0.01f), 0.1));
        var at = new Vector3(1f / 3, 1f / 3, 1);
        Assert.True(scene.HasReceiver(at, 10));
        var full = scene.Leak(at, 10);
        Assert.Equal(1, full.Samples);
        Assert.Equal(1, full.ReceiverTriangles);
        Assert.Equal(0.495, full.Lit, 12);
        Assert.Equal(0, full.Leak);
    }

    [Fact]
    public void LR6_presence_equals_full_query_across_poses_radii_and_spacing()
    {
        var scenes = new[] { Scene(Plane()), Scene(Plane(reverse: true)),
            new LightScene(new[] { (Plane(), (string[]?)null, 1), (Plane(5, true), (string[]?)null, 2) }) };
        foreach (var scene in scenes)
        foreach (var at in new[] { new Vector3(0, 0, 10), new Vector3(50, 0, 10), new Vector3(0, 0, -10), Vector3.Zero })
        foreach (double radius in new[] { -1d, 0, 5, 10, 40, 80 })
        foreach (double spacing in new[] { 8d, 32, 100 })
        {
            var full = scene.Leak(at, radius, spacing);
            Assert.Equal(full.Lit + full.Leak != 0, scene.HasReceiver(at, radius, spacing));
        }
    }

    [Fact]
    public void LR7_cancelled_query_cannot_report_absence()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => Scene(Plane()).HasReceiver(Vector3.UnitZ, 10, cancellationToken: cancel.Token));
    }

    [Fact]
    public void LR8_presence_traces_no_blocking_rays_and_exits_before_full_sampling()
    {
        var work = new LightSceneWork();
        var scene = new LightScene(new[] { (Plane(), (string[]?)null, 1) }, work);
        Assert.True(scene.HasReceiver(new(0, 0, 10), 80, 1));
        Assert.Equal(0, work.BlockingRays);
        long points = work.SamplePoints;
        Assert.Equal(1, work.ReceiverSamples);
        scene.Leak(new(0, 0, 10), 80, 1);
        Assert.True(work.BlockingRays > 1);
        Assert.True(work.SamplePoints > points * 2);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void LR9_legacy_spacing_inputs_keep_the_full_result(double spacing)
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var scene = Scene(Plane());
        var full = scene.Leak(new(0, 0, 10), 80, spacing, cancel.Token);
        var presence = scene.ReceiverPresence(new(0, 0, 10), 80, spacing, cancel.Token);
        Assert.Equal(full.Lit + full.Leak != 0, presence.Present);
        Assert.NotNull(presence.LegacyAreas);
        Assert.Equal(full.Lit, presence.LegacyAreas.Lit);
        Assert.Equal(full.Leak, presence.LegacyAreas.Leak);
    }

    [Fact]
    public async Task LR10_cancellation_interrupts_an_exhaustive_back_face_search()
    {
        var triangle = new TriangleSoup(new[] { Vector3.Zero, new Vector3(1_000_000, 0, 0), new Vector3(0, 1_000_000, 0) }, new[] { 0, 1, 2 });
        using var cancel = new CancellationTokenSource();
        var query = Task.Run(() => Scene(triangle).HasReceiver(new(1, 1, -1), 2_000_000, cancellationToken: cancel.Token));
        cancel.CancelAfter(TimeSpan.FromMilliseconds(20));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => { await query; });
    }

    [Fact]
    public void LR11_zero_spacing_fallback_preserves_a_pruned_query_without_enumerating_an_unbounded_grid()
    {
        var work = new LightSceneWork();
        var scene = new LightScene(new[] { (Plane(), (string[]?)null, 1) }, work);
        var presence = scene.ReceiverPresence(Vector3.UnitZ, 0, spacing: 0);
        Assert.False(presence.Present);
        Assert.NotNull(presence.LegacyAreas);
        Assert.Equal(0, presence.LegacyAreas.Lit + presence.LegacyAreas.Leak);
        Assert.Equal(1, work.LegacyFallbacks);
        Assert.Equal(0, work.SamplePoints);
    }

    [Fact]
    public void LR12_nan_radius_keeps_legacy_nan_totals_and_never_proves_absence()
    {
        var presence = Scene(Plane()).ReceiverPresence(new(0, 0, 10), double.NaN);
        Assert.True(presence.Present);
        Assert.NotNull(presence.LegacyAreas);
        Assert.True(double.IsNaN(presence.LegacyAreas.Lit + presence.LegacyAreas.Leak));
    }
}
