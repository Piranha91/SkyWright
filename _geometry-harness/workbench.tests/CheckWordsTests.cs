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

    [Fact]
    public void R69_the_finished_line_says_a_check_whose_counts_could_not_be_read()
    {
        var done = new PipeRun("done");
        var checks = new List<PipeCheck>
        {
            new(Check, "Overlapping objects", false, "done", done, done, null, "nothing found", 0),
            new("geometry.placement-contact", "Floating or sunken objects", false, "done", done, done, null, CheckCoverage.CountsUnread, 0),
        };
        var m = new PipeModel("done", 4, "done", checks, checks.Count, checks.Count, null, 900);
        Assert.Equal("No check found a clash between Mod and your load order. 1 check's counts could not be read.", StartPage.FinishedLine("Mod", m, 0, 0));
        Assert.Equal("Of the 2 checks, 1 found nothing and 1 whose counts could not be read.", StartPage.TallyLine(m, 0));
    }

    [Fact]
    public void R69_a_receipt_that_is_not_JSON_is_one_sentence_the_opener_shows()
    {
        var dir = Path.Combine(Path.GetTempPath(), "r69-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "geometry.object-overlap__combined.json");
            File.WriteAllText(path, "not json");
            var ex = Assert.Throws<InvalidOperationException>(() => BundleConflicts.ReceiptJson(path).Dispose());
            Assert.StartsWith("the scan's record of geometry.object-overlap (geometry.object-overlap__combined.json) is not readable (", ex.Message);
            Assert.EndsWith("); scan again to rewrite it.", ex.Message);
        }
        finally { Directory.Delete(dir, true); }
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
