using System.Text.Json;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>R113: why a check compared nothing names its most common reason in the modder's words, never the probe's
/// counter name ("most: NavcutOverCutNear" was possible for any probe's key).</summary>
[Trait("tier", "unit")]
public sealed class CheckCoverageWordsTests
{
    static string? Why(string unjudgeable) =>
        CheckCoverage.NothingComparedReason(JsonDocument.Parse($"[{{\"Population\":\"route obstacles\",\"Judged\":5,\"Compared\":0,\"Unjudgeable\":{unjudgeable}}}]").RootElement);

    [Fact]
    public void The_most_common_reason_is_said_in_words_never_as_its_key()
    {
        Assert.Equal("it compared no field: 4 fields could not be judged (most: near a navcut box where the result depends on how much ground is removed)",
                     Why("{\"NavcutOverCutNear\":3,\"NoNavmesh\":1}"));
        Assert.Equal("it compared no field: 2 fields could not be judged", Why("{\"SomeNewKey\":2}"));
        // R115: the route gate's keys for a navcut sphere near it and an unread shape
        Assert.Equal("it compared no field: 2 fields could not be judged (most: its shape could not be read)", Why("{\"ShapeUnread\":2}"));
        Assert.Equal("it compared no field: 2 fields could not be judged (most: near a navcut shape that is not a box)", Why("{\"NavcutNotModelled\":2}"));
        Assert.Equal("it compared no field: 2 fields could not be judged (most: its model was too large to read)", Why("{\"ShapeTooLarge\":2}"));   // R114
        Assert.Equal("it compared no field: 2 fields could not be judged (most: a field the plugins hold differently)", Why("{\"a field the plugins hold differently\":2}"));
        // R71: one field is one; the reason only in words
        Assert.Equal("it compared no field: 1 field could not be judged (most: no navmesh under it)", Why("{\"NoNavmesh\":1}"));
    }
}
