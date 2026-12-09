using System.Windows;
using System.Windows.Controls;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>R64: a finished check's tube, its Other issues line and the tally speak from one word source
/// (<see cref="CheckStatusWords.Word"/>), counting rows of any standing, in the default results choice.</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class CheckWordsTests
{
    const string Check = "geometry.object-overlap";

    static string LineOf(CheckStatus c, IReadOnlyDictionary<string, int>? held = null)
    {
        Exception? failed = null; string text = "";
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                var item = Shell.CheckItem(c, held ?? new Dictionary<string, int>());
                text = string.Concat(Descendants(item).OfType<System.Windows.Documents.Run>().Select(r => r.Text)) is { Length: > 0 } t ? t : ((TextBlock)item.Content).Text;
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "the check line did not build: " + failed);
        return text;
    }

    static string Said(string line) => line[(line.IndexOf(": ", StringComparison.Ordinal) + 2)..].Split(" · ")[0].TrimEnd(' ', '?');

    [Fact]
    public void R64_a_check_whose_rows_are_all_the_mods_own_says_so_in_the_default_choice()
    {
        // the default choice lists none of them (Rows 0), but counts them
        var c = new CheckStatus(Check, "ran", 0, null) { Own = 2, OwnShown = 0 };
        Assert.Equal("2 in the mod itself", Said(LineOf(c)));
    }

    [Fact]
    public void R64_rows_that_could_not_be_sorted_are_said_on_the_line_as_on_the_tube()
    {
        var c = new CheckStatus(Check, "ran", 0, null) { Unsorted = 226, UnsortedListed = false };
        Assert.Equal("226 could not be sorted", Said(LineOf(c)));
        var tube = new PipeCheck(Check, "Overlapping objects", false, "done", new PipeRun("done"), new PipeRun("done"), null, Found: 0) { Unsorted = 226 };
        Assert.Equal(("226 could not be sorted", false), ScanPipeline.DoneWord(tube));
    }

    [Fact]
    public void R64_rows_held_in_a_row_on_In_the_world_are_said_as_held()
    {
        var c = new CheckStatus(Check, "ran", 3, null);
        Assert.Equal("3 held in a row on In the world", Said(LineOf(c, new Dictionary<string, int> { [Check] = 3 })));
    }

    [Fact]
    public void R64_only_a_check_with_no_row_at_all_found_nothing()
    {
        Assert.Equal("nothing found", Said(LineOf(new CheckStatus(Check, "ran", 0, null))));
        Assert.Equal("4 to review, 2 in the mod itself", Said(LineOf(new CheckStatus(Check, "ran", 6, null) { Own = 2, OwnShown = 2 })));
    }

    static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }
}
