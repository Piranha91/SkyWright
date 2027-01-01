using HarnessShared;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Overlaps are listed deepest first, one whose depth was not measured after the measured ones, and a contact-thin one last
/// of its physical standing. None is dropped.</summary>
[Trait("tier", "unit")]
public sealed class OverlapDepthRankingTests
{
    static ConflictRow Row(string id, float? depth, string check = "geometry.object-overlap", PhysicalState physical = PhysicalState.Holds) =>
        new(id, check, "overlap", "A.esp", "B.esp", id, "000001:A.esp", "000002:B.esp", physical, "Cell", "Static", null, "Static", null,
            "calibrated-inference", null) { Depth = depth };

    static string[] Order(params ConflictRow[] rows) => ConflictRanking.Rank(rows, ClashMergeTests.Severity()).Select(r => r.Row.Identity).ToArray();

    [Fact]
    public void Overlaps_stand_deepest_first_then_unmeasured_then_contact_thin() =>
        Assert.Equal(["deep", "shallow", "unmeasured", "at-limit", "thin"],
            Order(Row("thin", .5f), Row("unmeasured", null), Row("shallow", OverlapDepth.Thin + 1), Row("at-limit", OverlapDepth.Thin), Row("deep", 53f)));

    [Fact]
    public void A_thin_overlap_comes_after_other_checks_rows_and_before_rows_that_no_longer_hold() =>
        Assert.Equal(["contact", "thin", "gone"],
            Order(Row("gone", 40f, physical: PhysicalState.Gone), Row("thin", 1f), Row("contact", 1f, "geometry.object-contact")));
}
