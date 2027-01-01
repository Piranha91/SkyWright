using System.Text.Json;
using Xunit;

namespace SkyWright.Engine.Tests;

[Trait("tier", "unit")]
public sealed class OcclusionPixelScoreTests
{
    static ShapeVisibility V(int visible, int band) => new(visible + 2, visible, 2, null)
        { Band = new(OcclusionPixelScore.Policy, band, null) };
    static OcclusionPixelRow R(string id, ShapeVisibility? v, bool culled = true) => new(id, culled, v);
    static OcclusionPixelResult Score(params OcclusionPixelRow[] rows) => OcclusionPixelScore.Score(rows, true);

    [Fact]
    public void Frozen_band_has_inclusive_first_exclusive_last_and_uses_exact_depth_comparison()
    {
        var own = Enumerable.Repeat(1f, 1200 * 1200).ToArray();
        var scene = Enumerable.Repeat(.5f, own.Length).ToArray();
        // Renderer rows: outside, first, last, outside; equal depth is visible, rear depth is hidden.
        own[261 * 1200] = .4f; own[262 * 1200] = .5f;
        own[937 * 1200] = .4f; own[938 * 1200] = .4f;
        own[500 * 1200] = .6f;
        var whole = ShapeVisibility.Compare(own, scene);
        Assert.Equal(4, whole.VisiblePixels); Assert.Equal(1, whole.HiddenPixels);
        var band = OcclusionPixelScore.FromDepth(own, scene, 1200, 1200, whole);
        Assert.True(band.Assessed); Assert.Equal(2, band.InBandPixels);
        Assert.False(OcclusionPixelScore.FromDepth(own, scene, 600, 2400, whole).Assessed);
        own[600 * 1200] = float.NaN;
        Assert.False(OcclusionPixelScore.FromDepth(own, scene, 1200, 1200, whole).Assessed);
    }

    [Fact]
    public void Tiny_positive_is_a_witness_and_shapes_sum_instead_of_screen_union()
    {
        var result = Score(R("a", V(4, 1)), R("b", V(4, 1)), R("drawn", V(50, 50), false));
        Assert.True(result.VisibleHiding); Assert.Equal(2, result.InBandPixels);
        Assert.Equal(8, result.WholeRasterPixels); Assert.Equal(20, result.NativePixels);
        Assert.Equal(1, result.LargestShapeInBandPixels); Assert.Equal(2, result.VisibleShapes);
    }

    [Fact]
    public void Visible_outside_band_is_assessed_but_not_a_band_witness()
    {
        var result = Score(R("a", V(10, 0)));
        Assert.True(result.Assessed); Assert.False(result.VisibleHiding);
        Assert.Equal(10, result.WholeRasterPixels); Assert.Equal(1, result.VisibleShapes);
    }

    [Fact]
    public void Missing_or_wrong_policy_is_unassessed_and_cannot_clear_the_plane()
    {
        foreach (var v in new ShapeVisibility?[] { null, new(2, 2, 0, null),
            V(2, 1) with { Band = new("different", 1, null) },
            V(2, 1) with { Band = new(OcclusionPixelScore.Policy, null, "read failed") },
            V(2, 3), V(2, -1), new(1, 2, 0, null) })
        {
            var result = Score(R("unknown", v));
            Assert.False(result.Assessed); Assert.False(result.VisibleHiding);
            Assert.Equal(1, result.UnassessedShapes); Assert.NotEmpty(result.Issues);
        }
    }

    [Fact]
    public void Duplicate_shape_and_incomplete_blockers_cannot_certify_a_witness()
    {
        Assert.False(Score(R("a", V(2, 1)), R("a", V(2, 1))).Assessed);
        var incomplete = OcclusionPixelScore.Score(new[] { R("a", V(2, 1)) }, false);
        Assert.False(incomplete.VisibleHiding); Assert.Equal(1, incomplete.InBandPixels);
        Assert.Contains("blocker", Assert.Single(incomplete.Issues));
    }

    static OcclusionPixelResult Open(params OcclusionPixelRow[] rows) => OcclusionPixelScore.Score(rows, false);
    static ShapeVisibility Zero(BlockerCheck? check) => new(7, 0, 7, null) { Blockers = check };

    [Fact]
    public void In_an_incomplete_scene_zero_counts_only_when_fixed_objects_hide_the_shape()
    {
        var hidden = Open(R("a", Zero(new(0, null, "Bridge"))));
        Assert.True(hidden.Assessed); Assert.False(hidden.VisibleHiding);
        var door = Open(R("a", Zero(new(3, "Gate", null))));
        Assert.False(door.Assessed); Assert.Contains("Gate", Assert.Single(door.Issues));
        // pixels outside the scored band are no witness, and the band alone decides the zero
        Assert.False(Open(R("a", V(2, 0) with { Blockers = new(1, "Gate", null) })).Assessed);
        Assert.False(Open(R("a", Zero(null))).Assessed);
        // a gate hides it just as well in a scene that was fully drawn
        Assert.False(Score(R("a", Zero(new(3, "Gate", null)))).Assessed); Assert.True(Score(R("a", Zero(null))).Assessed);
        Assert.False(Open(R("a", Zero(new(null, null, null)))).Assessed);
    }

    [Fact]
    public void In_an_incomplete_scene_visible_pixels_count_only_when_nothing_undrawn_may_hide_them()
    {
        Assert.True(Open(R("a", V(2, 1) with { Blockers = new(1, null, null) })).VisibleHiding);
        var bridge = Open(R("a", V(2, 1) with { Blockers = new(1, null, "Bridge") }));
        Assert.False(bridge.Assessed); Assert.False(bridge.VisibleHiding); Assert.Contains("Bridge", Assert.Single(bridge.Issues));
        Assert.False(Open(R("a", V(2, 1) with { Blockers = new(0, null, null) })).Assessed);
    }

    [Fact]
    public void A_certainly_visible_shape_settles_the_view_but_a_failed_measurement_still_refuses()
    {
        var seen = V(2, 1) with { Blockers = new(1, null, null) };
        var mixed = Open(R("a", seen), R("b", Zero(new(3, "Gate", null))));
        Assert.True(mixed.VisibleHiding); Assert.Equal(1, mixed.InBandPixels);
        Assert.False(Open(R("a", seen), R("b", null)).Assessed);
    }

    [Theory]
    [InlineData(500, 0, 50, true)]      // between the eye and the target
    [InlineData(500, 200, 50, false)]   // beside the sight lines
    [InlineData(900, 130, 50, true)]    // the sight lines widen towards the target
    [InlineData(100, 130, 50, false)]   // the same offset near the eye is clear of them
    [InlineData(-200, 0, 50, false)]    // behind the eye
    [InlineData(1400, 0, 50, false)]    // behind the target
    public void An_undrawn_object_matters_only_across_the_sight_lines(float along, float aside, float radius, bool covers)
        => Assert.Equal(covers, BlockerCheck.MayCover(default, new(new(1000, 0, 0), 100), new(new(along, aside, 0), radius)));

    [Fact]
    public void An_unknown_extent_may_cover()
    {
        Assert.True(BlockerCheck.MayCover(default, new(new(1000, 0, 0), 100), null));
        Assert.True(BlockerCheck.MayCover(default, null, new(new(-5000, 0, 0), 1)));
    }

    [Fact]
    public void Valid_zero_does_not_need_a_mask_but_failed_measurement_cannot_use_shortcut()
    {
        var zero = new ShapeVisibility(7, 0, 7, null);
        Assert.True(Score(R("zero", zero)).Assessed);
        Assert.Equal(0, OcclusionPixelScore.Zero(zero, 1200, 1200).InBandPixels);
        foreach (var bad in new[] { zero with { Issue = "query failed" }, zero with { VisiblePixels = 1 },
            zero with { HiddenPixels = 6 }, new(-1, 0, -1, null) })
            Assert.False(OcclusionPixelScore.Zero(bad, 1200, 1200).Assessed);
        Assert.False(OcclusionPixelScore.Zero(zero, 1200, 676).Assessed);
    }

    [Fact]
    public void Legacy_visibility_serialization_gains_no_null_band_field()
    {
        Assert.Equal("{\"RasterPixels\":7,\"VisiblePixels\":0,\"HiddenPixels\":7,\"Issue\":null,\"Assessed\":true}",
            JsonSerializer.Serialize(new ShapeVisibility(7, 0, 7, null)));
        Assert.Contains("\"Band\":", JsonSerializer.Serialize(V(1, 1)));
    }
}
