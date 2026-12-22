using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>S0fix part 4: plan 10R.6's "needed among plugin changes" sentence, and the seat side-opening row the in-between
/// seat case (2c) reads.</summary>
public class AccessSeatAndMeshWordingTests
{
    static readonly RepairUnit Wall = new(RepairUnitKind.PlacedReference, "000B01:Walls.esp", "Walls.esp", UndoKind.ReferenceRemoved, "the wall from Walls.esp");

    [Fact]
    public void Needed_with_a_mesh_file_that_could_not_be_put_back_is_needed_among_plugin_changes_in_two_parts()
    {
        var one = AccessSentences.NeededAmongPluginChanges(Wall, [RepairUnit.MeshFile("Chairs HD", @"Meshes\Furniture\Chair.nif")]);
        Assert.Equal("the wall from Walls.esp is needed among plugin changes: with every other plugin change undone and this one kept, the use stays out of reach.", one.Established);
        Assert.Equal(@"Chairs HD's replacement of furniture\chair.nif differs between the two load orders and could not be put back to the earlier file, " +
                     "so whether the wall from Walls.esp is still needed with the earlier file depends on that file's shape.", one.StillOpen);
        var two = AccessSentences.NeededAmongPluginChanges(Wall, [RepairUnit.MeshFile("A", "a.nif"), RepairUnit.MeshFile("B", "b.nif")]);
        Assert.StartsWith("A's replacement of a.nif and B's replacement of b.nif differ between", two.StillOpen);
        Assert.EndsWith("depends on those files' shape.", two.StillOpen);
        foreach (var s in new[] { one, two }) Assert.Null(AccessWording.Problem(s));
    }

    [Fact]
    public void Needed_among_plugin_changes_is_refused_for_a_mesh_file_without_mesh_files_kept_or_with_another_unit_kept()
    {
        var mesh = RepairUnit.MeshFile("Chairs HD", "chair.nif");
        Assert.Throws<ArgumentException>(() => AccessSentences.NeededAmongPluginChanges(mesh, [mesh]));
        Assert.Throws<ArgumentException>(() => AccessSentences.NeededAmongPluginChanges(Wall, []));
        Assert.Throws<ArgumentException>(() => AccessSentences.NeededAmongPluginChanges(Wall, [mesh, Wall]));
        Assert.Throws<ArgumentException>(() => AccessSentences.NeededAmongPluginChanges(Wall with { Label = null }, [mesh]));
    }

    [Fact]
    public void The_seat_side_opening_row_is_open_in_the_shipped_file_and_declared_open_in_the_test_file()
    {
        var shipped = AccessCalibration.ReadFile(AccessCalibrationTests.ShippedPath).Entry(AccessBehaviours.SeatSideOpening);
        var test = AccessCalibration.ReadFile(AccessCalibrationTests.TestPath(), allowTest: true).Entry(AccessBehaviours.SeatSideOpening);
        foreach (var e in new[] { shipped, test })
        {
            Assert.Equal("open", e.Status);
            Assert.Equal(new AccessBand(null, false, null, false), e.Band);
        }
        Assert.Contains("100 by 34", shipped.Known);
        Assert.Contains("370 by 370", shipped.Known);
    }

    [Fact]
    public void The_seat_side_opening_row_cites_the_reviewers_seat_observations_and_their_four_games_and_says_what_was_seen()
    {
        var shipped = AccessCalibration.ReadFile(AccessCalibrationTests.ShippedPath).Entry(AccessBehaviours.SeatSideOpening);
        Assert.Contains(shipped.Evidence, e => e.Contains("Interaction.md", StringComparison.Ordinal));
        foreach (var game in new[] { "useF1", "useF2b", "useS1", "useS2b" })
            Assert.Contains(shipped.Evidence, e => e.Contains($"/interact/{game}/", StringComparison.Ordinal));
        Assert.Contains("aimed from the west side and sat down", shipped.Known);
        Assert.Contains("moved through the box", shipped.Known);
        Assert.Contains("the NPC came in from the east", shipped.Known);
        Assert.Contains("only that the seat is not enclosed", shipped.Known);
        Assert.DoesNotContain("96 by 40", shipped.Known);
        Assert.Equal("open", shipped.Status);
    }
}
