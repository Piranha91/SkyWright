using System.Numerics;
using Xunit;

namespace SkyWright.Engine.Tests;

public sealed class DragonWingRoofTests
{
    static readonly TriangleSoup Roof = new([new(-2,-2,0),new(2,-2,0),new(0,2,0)], [0,1,2]);
    static readonly TriangleSoup Wing = new([new(-1,0,-1),new(1,0,-1),new(0,0,1)], [0,1,2]);
    static readonly WingRoofReading Start = new(DragonWingRoof.DefaultSite, DragonWingRoof.Actor,
        DragonWingRoof.DefaultRoof, WingRoofState.NotMeasured, "");

    [Fact]
    public void Only_a_crossing_warns_and_moving_the_same_roof_clears_it()
    {
        var wing = new PairFrame.Member(Wing, new(24000,-9600,-3400), default, 1);
        var roof = new PairFrame.Member(Roof, wing.Pos, default, 1);
        var hit = DragonWingRoof.Measure(Start, wing, roof, default);
        Assert.Equal(WingRoofState.Crossing, hit.State);
        Assert.Equal(1, hit.Contact!.CrossingPairs);
        var away = DragonWingRoof.Measure(Start, wing, roof with { Pos = new(24000,-9600,-3350) }, default);
        Assert.Equal(WingRoofState.NoCrossing, away.State);
        Assert.Equal(0, away.Contact!.CrossingPairs);
        var coincident = DragonWingRoof.Measure(Start, roof, roof, default);
        Assert.Equal(WingRoofState.NoCrossing, coincident.State);
        Assert.True(coincident.Contact!.CoplanarPairs > 0);
    }

    [Fact]
    public void Zero_crossings_in_idle_poses_cannot_establish_clearance()
    {
        var at = new PairFrame.Member(Wing, default, default, 1);
        var away = new PairFrame.Member(Roof, new(0, 0, 50), default, 1);
        var zero = DragonWingRoof.Measure(Start, at, away, default) with { AlternateCrossingPairs = 0 };
        var centered = DragonWingRoof.SelectReading([("Centered on the marker", at, zero)]);
        Assert.Equal(WingRoofState.NotMeasured, centered.State);
        Assert.Null(centered.Contact);
        Assert.Null(centered.AlternateCrossingPairs);
        Assert.Contains("not measured", centered.Summary);
        Assert.Contains("Whiterun", centered.Reason);
        var sample = Assert.Single(centered.Samples!);
        Assert.Equal(WingRoofState.NoCrossing, sample.State);
        Assert.Equal(0, sample.CrossingPairs);
        Assert.Equal(0, sample.AlternateCrossingPairs);

        var stillAway = at with { Pos = new(0, 0, 2) };
        var miss = DragonWingRoof.Measure(Start, stillAway, away, default) with { AlternateCrossingPairs = 0 };
        var misses = DragonWingRoof.SelectReading([("Center", at, zero), ("Recorded", stillAway, miss)]);
        Assert.Equal(WingRoofState.NotMeasured, misses.State);
        Assert.Equal(2, misses.Samples!.Count);
    }

    [Fact]
    public void Recorded_crossing_still_warns_after_a_centered_miss()
    {
        var at = new PairFrame.Member(Wing, default, default, 1);
        var roof = new PairFrame.Member(Roof, new(0, 0, 50), default, 1);
        var moved = at with { Pos = roof.Pos };
        var zero = DragonWingRoof.Measure(Start, at, roof, default) with { AlternateCrossingPairs = 0 };
        var hit = DragonWingRoof.Measure(Start, moved, roof, default) with { AlternateCrossingPairs = 1 };
        var warning = DragonWingRoof.SelectReading([("Center", at, zero), ("Recorded", moved, hit)]);
        Assert.Equal(WingRoofState.Crossing, warning.State);
        Assert.Equal(1, warning.Contact!.CrossingPairs);
        Assert.Equal(2, warning.Samples!.Count);
    }

    [Fact]
    public void Whiterun_capture_applies_only_at_the_recorded_marker_transform_and_scale()
    {
        var site = new DragonSite(DragonWingRoof.DefaultSite, "0138C0:Skyrim.esm", "Ground landing", null, "Skyrim.esm",
            "Skyrim.esm", "01A270:Skyrim.esm", "01A26F:Skyrim.esm", null, new(23699.916f,-9630.178f,-3425.5261f),
            new(0,0,1.9831903f), 1, "Enabled at load", null, [], [], [], false, null, []);
        Assert.True(DragonWingRoof.RecordedPlacementsApply(site, 1));
        Assert.False(DragonWingRoof.RecordedPlacementsApply(site with { Position = new(23698,-9630,-3425) }, 1));
        Assert.False(DragonWingRoof.RecordedPlacementsApply(site with { Rotation = default(Vec3) }, 1));
        Assert.False(DragonWingRoof.RecordedPlacementsApply(site with { Worldspace = "Elsewhere" }, 1));
        Assert.False(DragonWingRoof.RecordedPlacementsApply(site, 1.5f));
    }

    [Fact]
    public void Missing_wing_surface_cannot_clear_a_roof()
    {
        var reading = DragonWingRoof.Measure(Start, new(TriangleSoup.Empty, default, default, 1), new(Roof, default, default, 1), default);
        Assert.Equal(WingRoofState.NotMeasured, reading.State);
        Assert.Null(reading.Contact);
    }
}
