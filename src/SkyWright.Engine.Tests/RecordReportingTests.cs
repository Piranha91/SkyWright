using SkyWright.Engine;
using Xunit;

public class RecordReportingTests
{
    [Theory]
    [InlineData("PlacedObject", "Placement", true)]
    [InlineData("PlacedNpc", "Placement.Position", true)]
    [InlineData("REFR", "Placement.Rotation.Z", true)]
    [InlineData("ACHR", "XSCL", true)]
    [InlineData("PlacedObject", "Scale", true)]
    [InlineData("PlacedObject", "Position", true)]
    [InlineData("Static", "Scale", false)]
    [InlineData("Cell", "Placement", false)]
    [InlineData("PlacedObject", "Primitive.Scale", false)]
    [InlineData("PlacedObject", "Ownership", false)]
    [InlineData("PlacedObject", "NavigationDoorLink", false)]
    [InlineData(null, "Placement.Position", true)]
    public void Only_placed_transform_lost_edits_are_evidence(string? type, string field, bool expected)
    {
        Assert.Equal(expected, RecordReporting.ContextOnly("LOST-EDIT", type, field));
        Assert.False(RecordReporting.ContextOnly("MISSING-ASSET", type, field));
    }

    [Fact]
    public void Mixed_paths_preserve_a_separate_property()
    {
        Assert.False(RecordReporting.ContextOnly("LOST-EDIT", "REFR", "Placement", ["Placement.Position", "Primitive.Bounds"]));
        Assert.True(RecordReporting.ContextOnly("LOST-EDIT", "REFR", null, ["Placement.Position", "Placement.Rotation"]));
    }
}
