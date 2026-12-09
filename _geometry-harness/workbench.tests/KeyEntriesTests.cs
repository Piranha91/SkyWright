using Mutagen.Bethesda.Plugins;
using Workbench;
using Xunit;
using GlVec3 = OpenTK.Mathematics.Vector3;

namespace WorkbenchTests;

/// <summary>P18 and P22: the key's entries for the Markers layer and the cell borders.</summary>
public sealed class KeyEntriesTests
{
    static IReadOnlyList<FormKey> N(int n) => Enumerable.Range(1, n).Select(i => FormKey.Factory($"{i:X6}:Test.esp")).ToList();

    [Fact]
    public void P18_one_entry_per_kind_and_way_and_editor_ids_keep_their_names()
    {
        var groups = new[]
        {
            new MarkerGizmos.ColourGroup("Activator marker", new GlVec3(0.2f, 0.9f, 0.1f), false, N(10)),   // two model colours
            new MarkerGizmos.ColourGroup("Activator marker", new GlVec3(0.1f, 0.2f, 0.8f), false, N(3)),
            new MarkerGizmos.ColourGroup("COCMarkerHeading", new GlVec3(0.1f, 0.6f, 0.9f), false, N(5)),
            new MarkerGizmos.ColourGroup("Furniture marker", new GlVec3(0.5f, 0.5f, 0.5f), false, N(47)),  // a model
            new MarkerGizmos.ColourGroup("Furniture marker", MarkerGizmos.MarkerColour, false, N(3)),        // a stem
            new MarkerGizmos.ColourGroup("Furniture marker", MarkerGizmos.NoModelColour, false, N(2)),       // a diamond
        };
        var words = MarkerGizmos.KeyEntries(groups, new HashSet<string> { "COCMarkerHeading" }).Select(e => e.Words).ToList();
        Assert.Equal(new[]
        {
            "activator marker (13)",
            "COCMarkerHeading (editor marker) (5)",
            "furniture marker, drawn from its model (47)",
            "furniture marker, model not drawn (3)",
            "furniture marker, nothing of its own to draw (2)",
        }, words);
        // the merged entry's swatch is its most-used colour
        Assert.Equal(new GlVec3(0.2f, 0.9f, 0.1f), MarkerGizmos.KeyEntries(groups, new HashSet<string>())[0].First.Colour);
    }

    [Fact]
    public void P22_the_cell_borders_have_an_entry_for_each_thing_they_draw()
    {
        string W(bool o, bool t, bool f) => string.Join(" | ", CellBorders.KeyEntries(o, t, f).Select(e => e.Words));
        Assert.Equal("white line: a cell's border", W(true, false, false));
        Assert.Equal("white line: a cell's border | white dashes: a cell's border where something stands in front", W(true, true, false));
        Assert.Equal("white line: a cell's border | faint wall: the cell fence", W(true, false, true));
        Assert.Equal("", W(false, true, false));
        var dashes = CellBorders.KeyEntries(true, true, false)[1];
        Assert.True(dashes.Dashed);
        Assert.True(CellBorders.KeyEntries(true, false, true)[1].Fill);
    }
}
