using System.Numerics;
using System.Text.Json;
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
        Assert.True(m.Facing!.Front > 0);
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
        Assert.Null(m.Areas);
        Assert.True(m.ZeroAreasProven);
        var light = m.Apply(Light(), _ => "surface");
        Assert.True(light.AreasMeasured);
        Assert.Equal(0, light.Lit);
        Assert.Equal(0, light.Leak);
        Assert.Equal(1, work.ReceiverQueries);
        Assert.Equal(0, work.AreaQueries);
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

    static LightCheckSides Sides() => new(new Dictionary<string, LightSide> { ["Light.esp"] = LightSide.Selection }, new Dictionary<string, string>());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LM9_zero_facing_hits_can_still_have_a_receiver_including_a_fully_blocked_one(bool blocked)
    {
        TriangleSoup Triangle(float z, bool reverse) => new(new[] { new Vector3(0, 0, z), new Vector3(1, 0, z), new Vector3(0, 1, z) },
            reverse ? new[] { 0, 2, 1 } : new[] { 0, 1, 2 });
        var parts = new List<(TriangleSoup, string[]?, int)> { (Triangle(0, false), null, 1) };
        if (blocked) parts.Add((Triangle(5, true), null, 2));
        var scene = new LightScene(parts);
        var at = new Vector3(1f / 3, 1f / 3, 10);
        var work = new LightCheckWork();
        var m = LightCheckMeasurementRequest.Decisions().Measure(scene, Light().Key, at, 20, work);
        var full = scene.Leak(at, 20);
        Assert.Equal(0, m.Facing!.Front + m.Facing.Back);
        Assert.True(m.ReceiverPresent);
        Assert.Null(m.Areas);
        Assert.Equal(1, work.ReceiverQueries);
        Assert.Equal(0, work.AreaQueries);
        Assert.True(blocked ? full.Leak > 0 && full.Lit == 0 : full.Lit > 0 && full.Leak == 0);
        Assert.False(LightCheck.LightsNothing(m.Apply(Light(), _ => "surface")));
        Assert.Null(LightCheck.BehindWall(m.Apply(Light(), _ => "surface")));
    }

    [Fact]
    public void LD1_only_combined_positive_predicates_request_counterfactual_geometry()
    {
        var healthy = Light() with { Facing = new(64, 60, 0, 4), Lit = 100 };
        var wall = healthy with { Key = "wall", Facing = new(64, 10, 40, 14) };
        var empty = healthy with { Key = "empty", Facing = new(64, 0, 0, 64), Lit = 0 };
        var unknown = healthy with { Key = "unknown", Facing = new(64, 1, 2, 61) };
        var combined = new LightCheckReading(Array.Empty<string>()).Add(healthy).Add(wall).Add(empty).Add(unknown)
            .Add(wall with { Key = "context", Subject = false }).Add(wall with { Key = "disabled", Enabled = false });
        var request = LightCheck.CounterfactualMeasurements(combined, Sides(), LightSide.Base);
        Assert.False(request.NeedsFacing(healthy.Key));
        Assert.False(request.NeedsFacing(unknown.Key));
        Assert.False(request.NeedsFacing("context"));
        Assert.False(request.NeedsFacing("disabled"));
        Assert.True(request.NeedsFacing(wall.Key));
        Assert.True(request.NeedsFacing(empty.Key));
    }

    [Fact]
    public void LD2_no_request_needs_no_scene_and_cannot_manufacture_measurements()
    {
        var work = new LightCheckWork();
        var request = LightCheckMeasurementRequest.Decisions(facingKeys: Array.Empty<string>());
        var m = request.Measure(null, Light().Key, Vector3.UnitZ, 80, work);
        Assert.Null(m.Facing);
        Assert.Null(m.ReceiverPresent);
        Assert.Null(m.Areas);
        Assert.Equal(0, work.FacingQueries + work.ReceiverQueries + work.AreaQueries);
        Assert.Throws<InvalidOperationException>(() => LightCheckMeasurementRequest.Full.Measure(null, Light().Key, Vector3.UnitZ, 80, work));
    }

    [Fact]
    public void LD3_candidate_area_is_requested_only_in_the_lights_own_arrangement()
    {
        var empty = Light() with { Facing = new(64, 0, 0, 64), Lit = 0 };
        var combined = new LightCheckReading(new[] { "Light.esp" }).Add(empty);
        foreach (var side in Enum.GetValues<LightSide>())
        {
            var request = LightCheck.CounterfactualMeasurements(combined, Sides(), side);
            Assert.True(request.NeedsFacing(empty.Key));
            Assert.Equal(side == LightSide.Selection, request.NeedsAreas(empty.Key));
        }
    }

    [Fact]
    public void LD4_healthy_four_arrangement_fixture_keeps_results_with_one_facing_and_no_area_query()
    {
        var scene = Plane();
        LightCheckReading Read(LightCheckMeasurementRequest request, LightCheckWork work) => new LightCheckReading(new[] { "Light.esp" })
            .Add(request.Measure(scene, Light().Key, Vector3.UnitZ, 80, work).Apply(Light(), _ => "surface"));
        var oldWork = new LightCheckWork();
        var full = Enumerable.Range(0, 4).Select(_ => Read(LightCheckMeasurementRequest.Full, oldWork)).ToArray();
        var newWork = new LightCheckWork();
        var c = Read(LightCheckMeasurementRequest.Decisions(), newWork);
        var d = Read(LightCheck.CounterfactualMeasurements(c, Sides(), LightSide.Base), newWork);
        var s = Read(LightCheck.CounterfactualMeasurements(c, Sides(), LightSide.Selection), newWork);
        var r = Read(LightCheck.CounterfactualMeasurements(c, Sides(), LightSide.Rest), newWork);
        var expected = LightCheck.Evaluate("scene", false, full[0], full[1], full[2], full[3], Sides());
        var actual = LightCheck.Evaluate("scene", false, d, s, r, c, Sides());
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));
        Assert.Equal(4, oldWork.FacingQueries);
        Assert.Equal(4, oldWork.AreaQueries);
        Assert.Equal(1, newWork.FacingQueries);
        Assert.Equal(0, newWork.ReceiverQueries);
        Assert.Equal(0, newWork.AreaQueries);
    }
}
