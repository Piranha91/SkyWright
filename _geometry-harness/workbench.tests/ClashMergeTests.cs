using HarnessShared;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Piranha's item 34, one clash, one row: a row of the switch-on check that names the same two placed objects in
/// the same cell as an overlap row is the same clash. It folds into the overlap row (the overlap is there in the load order
/// the game starts with: overlapprobe's emit says State baseline) and is counted once everywhere; a clash that exists only
/// after the switch keeps its own row. The shapes are those of WhiterunPLainsDistrict03 in the Skyrim Sewers scan
/// (C:/hc-runs/2026-12-07-feedback-fixes/STATUS.md, Batch B): 14 overlap pairs, 13 of them also switch-on rows.</summary>
[Trait("tier", "unit")]
public sealed class ClashMergeTests
{
    const string Cell = "0094B2:Skyrim.esm", OtherCell = "0094B3:Skyrim.esm", Scaffold = "259CA7:SurWR.esp";
    const string Overlap = "geometry.object-overlap", State = "state.conditional-geometry";

    static RankedRow Row(int rank, string check, string kind, string refKey, string other, string cell, string summary) =>
        new(rank, new ConflictRow($"row-{rank}", check, kind, "SurWR.esp", "SkyrimSewers.esp", summary, refKey, other, PhysicalState.Holds, cell,
                                  "Static", "S", "Static", "O", "calibrated-inference", true), true, 0, "", 0, "", 0, "", 0, "");

    static SceneKeyPolicy Policy() => SceneKeyPolicy.Load(ReviewSpeedPart2Tests.ScenePolicy());
    static (Decision?, DecisionMatch) Undecided(RankedRow r) => (null, new DecisionMatch(Standing.Undecided, "undecided"));

    // the overlap row names the Sewers static first; the switch-on row names the scaffold first (the host that leaves)
    static readonly RankedRow[] Rows =
    {
        Row(1, Overlap, "OVERLAP", "06AABB:SkyrimSewers.esp", Scaffold, Cell, "crossing, 25 triangle pairs"),
        Row(2, Overlap, "OVERLAP", "036228:SkyrimSewers.esp", Scaffold, Cell, "crossing, 9 triangle pairs"),
        Row(3, State, "STATE-CONTACT@2BA380:SurWR.esp@Unknown", Scaffold, "06AABB:SkyrimSewers.esp", Cell, "the scaffold leaves with the switch; sunk 18.4u"),
        // only after a switch: no overlap row names this pair
        Row(4, State, "STATE-CONTACT@2BA380:SurWR.esp@Unknown", Scaffold, "06AABC:SkyrimSewers.esp", Cell, "only after the switch"),
        // the same two objects in another cell is another clash
        Row(5, State, "STATE-CONTACT@2BA380:SurWR.esp@Unknown", Scaffold, "06AABB:SkyrimSewers.esp", OtherCell, "in the next cell"),
    };

    [Fact]
    public void A_switch_on_row_of_the_same_two_objects_in_the_same_cell_folds_into_the_overlap_row()
    {
        var folded = ClashMerge.Fold(Rows, Policy());
        Assert.Equal(new[] { 1, 2, 4, 5 }, folded.Select(r => r.Rank));
        var merged = folded.Single(r => r.Rank == 1);
        Assert.Equal(Overlap, merged.Row.CheckId);                                   // listed under Overlap
        Assert.Equal(new[] { 3 }, merged.Also.Select(a => a.Rank));                   // holding the switch-on finding
        Assert.Empty(folded.Single(r => r.Rank == 2).Also);                           // the 14th pair has no switch-on row
        Assert.Equal(" · also after a switch", ClashMerge.Tag(merged, Policy()));
        Assert.Equal("", ClashMerge.Tag(folded.Single(r => r.Rank == 2), Policy()));
        // the bundle's rows are not changed: folding reads them, and folding again changes nothing
        Assert.Equal(5, Rows.Length);
        Assert.Empty(Rows[0].Also);
        Assert.Equal(folded.Select(r => (r.Rank, r.Also.Count)), ClashMerge.Fold(folded, Policy()).Select(r => (r.Rank, r.Also.Count)));
        // with no grouping data nothing is folded
        Assert.Same(Rows, ClashMerge.Fold(Rows, null));
    }

    [Fact]
    public void Each_clash_is_counted_once_in_its_section_and_its_scene_and_opens_in_one_scene()
    {
        var folded = ClashMerge.Fold(Rows, Policy());
        var v = ReviewList.BuildScenesView(folded, Array.Empty<RankedFinding>(), Policy(), Undecided, false, includeFindingsOnly: false);
        Assert.Equal(2, v.Scenes.Count);                                              // the two cells
        var here = v.Scenes.Single(s => s.Scene.Cell == Cell);
        Assert.Equal(3, here.Rows.Count);                                             // 1 (with 3 in it), 2 and 4
        Assert.Contains("3 conflicts", here.Header);
        var items = ReviewList.Items(v, new Dictionary<int, RankedFinding>(), ReviewList.FindingsFoldAt, new HashSet<int>(), false, Policy());
        var sections = items.Where(i => i.Kind == "section").Select(i => i.Text).ToList();
        Assert.Contains(sections, s => s.EndsWith("(2)", StringComparison.Ordinal) && s.StartsWith(FindingWords.KindTitle("OVERLAP"), StringComparison.Ordinal));
        Assert.Equal(4, items.Count(i => i.Kind == "row"));                           // 3 here, 1 in the next cell: rank 3 has no line
        var mergedLine = items.Single(i => i.Kind == "row" && ((ReviewEntry)i.Tag!).Row.Rank == 1);
        Assert.EndsWith(" · also after a switch", mergedLine.Text);
        Assert.Contains("the scaffold leaves with the switch; sunk 18.4u", mergedLine.Tip);   // the other fact, in its own words
        Assert.Single(v.Scenes.SelectMany(s => s.Rows), e => e.Row.Rank == 1);        // the clash opens from one row in one scene
    }

    [Fact]
    public void A_merged_row_reads_resolved_only_when_every_finding_it_holds_does()
    {
        Assert.Equal("resolved", ClashMerge.Word("resolved", new[] { (State, "resolved") }));
        Assert.Equal("resolved", ClashMerge.Word("resolved", Array.Empty<(string, string)>()));
        Assert.Equal($"not called resolved: the same clash {ProbeNames.Of(State).ToLowerInvariant()} reads still there",
            ClashMerge.Word("resolved", new[] { (State, "still there") }));
        Assert.StartsWith("not called resolved", ClashMerge.Word("resolved", new[] { (State, "not re-checked (no switch map)") }));
        Assert.Equal("still there", ClashMerge.Word("still there", new[] { (State, "resolved") }));
    }
}
