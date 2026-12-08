using Mutagen.Bethesda.Plugins;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 57: the Records tab's Find keeps the references whose line holds the text, under their cells; cells are
/// named by editor ID or grid square with their ID after; "not drawn" reasons are plain words.</summary>
public sealed class RecordsFindTests
{
    static IReadOnlyList<TreeNode> Tree()
    {
        var a = FormKey.Factory("01A270:Skyrim.esm"); var b = FormKey.Factory("009732:Skyrim.esm");
        var refs = new[]
        {
            new SceneRefEntry(FormKey.Factory("00FCDC:SurWR.esp"), a, "WRHouseShack02"),
            new SceneRefEntry(FormKey.Factory("10D8C4:Skyrim.esm"), a, "DragonMarker", "marker"),
            new SceneRefEntry(FormKey.Factory("0A1B2C:Skyrim.esm"), b, "RockCliff01"),
        };
        return RecordsTree.Build("worldspace Tamriel", refs,
            c => RecordsTree.CellLine(c.ToString(), c == a ? "WhiterunPlainsDistrict03" : null, c == a ? (6, -3) : (5, -2), "(nearby, loaded)"),
            new HashSet<string>(), new Dictionary<string, IReadOnlyList<string>>());
    }

    [Fact]
    public void FindKeepsTheMatchingReferencesUnderTheirCells()
    {
        var all = Tree();
        Assert.Equal(3, RecordsTree.Walk(RecordsTree.Filter(all, "")).Count(n => n.Kind == "ref"));
        var house = RecordsTree.Filter(all, "shack");
        Assert.Equal(new[] { "00FCDC:SurWR.esp" }, RecordsTree.Walk(house).Where(n => n.Kind == "ref").Select(n => n.Key));
        Assert.Single(RecordsTree.Walk(house), n => n.Kind == "cell");
        Assert.Single(RecordsTree.Walk(RecordsTree.Filter(all, "surwr.esp")), n => n.Kind == "ref");          // by plugin
        Assert.Single(RecordsTree.Walk(RecordsTree.Filter(all, "0A1B2C")), n => n.Kind == "ref");             // by form ID
        Assert.Equal(2, RecordsTree.Walk(RecordsTree.Filter(all, "WhiterunPlains")).Count(n => n.Kind == "ref")); // a cell keeps its own
        Assert.Empty(RecordsTree.Filter(all, "nothing like this"));
    }

    [Fact]
    public void CellsHaveNamesAndReasonsArePlainWords()
    {
        var labels = RecordsTree.Walk(Tree()).Where(n => n.Kind == "cell").Select(n => n.Label).ToList();
        Assert.Contains("WhiterunPlainsDistrict03 (6, -3)  [01A270:Skyrim.esm]  (nearby, loaded)", labels);
        Assert.Contains("unnamed cell (5, -2)  [009732:Skyrim.esm]  (nearby, loaded)", labels);
        var marker = RecordsTree.Walk(Tree()).Single(n => n.Key == "10D8C4:Skyrim.esm");
        Assert.EndsWith("(not drawn: an editor marker)", marker.Label);
        Assert.DoesNotContain(RecordsTree.Walk(Tree()), n => n.Label.Contains("loaded ring") || n.Label.Contains("[not drawn"));
    }
}

/// <summary>Corrections A5 and A6 to item 57: a record reads name first, ID after, as the Overlap rows and the key do; the
/// worldspace is named as cells are; and Find says, with one click to see them, the matches "show only records in a
/// conflict" hides.</summary>
public sealed class RecordsFindCorrectionTests
{
    static IReadOnlyList<TreeNode> Tree(params string[] conflicts)
    {
        var a = FormKey.Factory("01A270:Skyrim.esm");
        var refs = new[]
        {
            new SceneRefEntry(FormKey.Factory("00FCDC:SurWR.esp"), a, "WRHouseShack02"),
            new SceneRefEntry(FormKey.Factory("036228:SkyrimSewers.esp"), a, "SSewersManholeRim01"),
        };
        return RecordsTree.Build(RecordsTree.WorldspaceLine("01A26F:Skyrim.esm", "WhiterunWorld"), refs,
            c => RecordsTree.CellLine(c.ToString(), "WhiterunPlainsDistrict03", (6, -3), "(nearby, loaded)"),
            new HashSet<string>(conflicts, StringComparer.OrdinalIgnoreCase), new Dictionary<string, IReadOnlyList<string>>());
    }

    [Fact]
    public void RecordsReadNameFirstAndTheWorldspaceIsNamed()
    {
        var walk = RecordsTree.Walk(Tree()).ToList();
        Assert.Contains(walk, n => n.Kind == "ref" && n.Label == "SSewersManholeRim01 036228:SkyrimSewers.esp");
        Assert.Equal("WhiterunWorld  [01A26F:Skyrim.esm]", walk.Single(n => n.Kind == "worldspace").Label);
        Assert.Equal("worldspace  [01A26F:Skyrim.esm]", RecordsTree.WorldspaceLine("01A26F:Skyrim.esm", null));
    }

    [Fact]
    public void FindSaysTheMatchesTheConflictTickHidesAndOneClickShowsThem()
    {
        Assert.Equal(("0 match here", "1 more outside conflicts"), RecordsTree.FindCount(0, 1));
        Assert.Equal(("1 record match", (string?)null), RecordsTree.FindCount(1, 0));
        Exception? failed = null; string? hiddenSaid = null, afterSaid = null, conflictSaid = null; bool clicked = false, tickAfter = true;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var was = Shell.OnlyConflictRecords; var wasTree = Shell.Tree;
            try
            {
                Shell.OnlyConflictRecords = true;
                Shell.FillTree(Tree("036228:SkyrimSewers.esp"));
                conflictSaid = Shell.SearchRecords("manhole");             // a match in a conflict: no link
                hiddenSaid = Shell.SearchRecords("shack");                 // the house Piranha looked for: in no conflict
                clicked = Shell.ShowFindOutsideConflicts();
                afterSaid = Shell.FindCountText;
                tickAfter = Shell.OnlyConflictRecords;
            }
            catch (Exception ex) { failed = ex; }
            finally { Shell.SearchRecords(""); Shell.OnlyConflictRecords = was; Shell.FillTree(wasTree); }
        });
        Assert.Null(failed);
        Assert.Equal("1 record match", conflictSaid);
        Assert.Equal("0 match here · 1 more outside conflicts", hiddenSaid);
        Assert.True(clicked);
        Assert.False(tickAfter);
        Assert.Equal("1 record match", afterSaid);
    }
}
