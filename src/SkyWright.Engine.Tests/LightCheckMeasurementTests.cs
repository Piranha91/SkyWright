using System.Numerics;
using HousecarlCore;
using Xunit;

namespace SkyWright.Engine.Tests;

public class LightCheckMeasurementTests
{
    static LightCheckLight Light() => new("000001:Light.esp", null, true, Vector3.UnitZ, 80, false);
    static LightScene Plane() => new(new[] { (new TriangleSoup(
        new[] { new Vector3(-100, -100, 0), new Vector3(100, -100, 0), new Vector3(0, 100, 0) }, new[] { 0, 1, 2 }), (string[]?)null, 1) });

    [Fact]
    public void LM1_unrequested_area_is_not_a_measured_zero()
    {
        var l = Light() with { Facing = new(64, 0, 0, 64), AreasMeasured = false };
        Assert.Throws<InvalidOperationException>(() => LightCheck.LightsNothing(l));
        Assert.Throws<InvalidOperationException>(() => LightCheck.BehindWall(l));
        Assert.False(LightCheck.LightsNothing(l with { ReceiverPresent = true }));
        Assert.True(LightCheck.LightsNothing(l with { ReceiverPresent = false }));
    }

    [Fact]
    public void LM2_any_facing_hit_avoids_both_receiver_and_area_queries()
    {
        var work = new LightCheckWork();
        var m = LightCheckMeasurementRequest.Decisions().Measure(Plane(), Light().Key, Vector3.UnitZ, 80, work);
        Assert.True(m.Facing.Front > 0);
        Assert.Null(m.Areas);
        Assert.Null(m.ReceiverPresent);
        Assert.Equal(1, work.FacingQueries);
        Assert.Equal(0, work.ReceiverQueries);
        Assert.Equal(0, work.AreaQueries);
        Assert.False(LightCheck.LightsNothing(m.Apply(Light(), i => "surface")));
    }

    [Fact]
    public void LM3_zero_hits_complete_absence_and_preserve_row_totals()
    {
        var work = new LightCheckWork();
        var empty = new LightScene(Array.Empty<(TriangleSoup, string[]?, int)>());
        var m = LightCheckMeasurementRequest.Decisions().Measure(empty, Light().Key, Vector3.UnitZ, 80, work);
        Assert.False(m.ReceiverPresent);
        Assert.NotNull(m.Areas);
        Assert.Equal(0, m.Areas.Lit);
        Assert.Equal(0, m.Areas.Leak);
        Assert.Equal(1, work.ReceiverQueries);
        Assert.Equal(1, work.AreaQueries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LM4_explicit_owner_area_and_diagnostic_requests_keep_full_partitions(bool diagnostic)
    {
        var scene = Plane();
        var request = diagnostic ? LightCheckMeasurementRequest.Full : LightCheckMeasurementRequest.Decisions(new[] { Light().Key });
        var work = new LightCheckWork();
        var m = request.Measure(scene, Light().Key, Vector3.UnitZ, 80, work);
        var full = scene.Leak(Vector3.UnitZ, 80);
        Assert.NotNull(m.Areas);
        Assert.Equal(full.Lit, m.Areas.Lit);
        Assert.Equal(full.Leak, m.Areas.Leak);
        Assert.Equal(full.LitByOwner, m.Areas.LitByOwner);
        Assert.Equal(1, work.AreaQueries);
        Assert.Equal(0, work.ReceiverQueries);
        Assert.Equal(diagnostic, request.Diagnostics);
    }

    [Fact]
    public void LM5_only_enabled_combined_subjects_that_light_nothing_request_owner_areas()
    {
        var zero = Light() with { Facing = new(64, 0, 0, 64), Lit = 0 };
        var c = new LightCheckReading(Array.Empty<string>()).Add(zero)
            .Add(zero with { Key = "context", Subject = false }).Add(zero with { Key = "disabled", Enabled = false })
            .Add(zero with { Key = "receiver", Lit = 1 }).Add(zero with { Key = "hits", Facing = new(64, 1, 0, 63) });
        Assert.Equal(new[] { zero.Key }, LightCheck.CounterfactualAreaKeys(c));
    }
}
