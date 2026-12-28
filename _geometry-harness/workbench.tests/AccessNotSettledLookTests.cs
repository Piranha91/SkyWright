using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>An interaction that is not settled is drawn neither as one that is blocked nor as one that was measured clear, its one
/// sentence is shown whole, and the count's own words say how many there are.</summary>
[Collection("Shell")]
public sealed class AccessNotSettledLookTests
{
    static readonly HashSet<string> Nothing = [];

    [Fact]
    public void The_lines_about_interactions_not_settled_are_a_kind_of_their_own()
    {
        var v = AccessSaved.SeatsReopened();
        var open = AccessTally.NotSettled(v, AccessFilter.None);
        Assert.Equal(open.Groups.Select(g => g.Words.Text).Prepend(open.Words),
                     AccessLines.Of(v, Nothing).Where(l => l.Kind.ToString() == "NotSettled").Select(l => l.Text));
    }

    [Fact]
    public void They_look_like_neither_a_blocked_nor_a_clear_interaction_and_are_shown_whole()
    {
        using var g = AccessSaved.SeatsBundle();
        var results = AccessSaved.Open(g).In(ReportMode.LoadOrder);
        var v = results.Access!;
        var reason = Assert.Single(v.NotSettled).Words.Text;
        var list = (ListBox)typeof(Shell).GetField("ConflictList", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
        Exception? failed = null; var look = new Dictionary<string, (Color Ink, Color Edge, double Left, string Text, TextWrapping Wrap, TextTrimming Trim, double Most)>();
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var before = (Shell.Bundle, Shell.Ranked, Shell.Findings);
            try
            {
                Shell.Bundle = results; Shell.Ranked = []; Shell.Findings = [];
                Shell.FillConflicts();
                foreach (var item in list.Items.OfType<ListBoxItem>().Where(i => i.Tag is AccessLine))
                {
                    var l = (AccessLine)item.Tag; var t = (TextBlock)item.Content;
                    var seen = (((SolidColorBrush)item.Foreground).Color, (item.BorderBrush as SolidColorBrush)?.Color ?? Colors.Transparent, item.BorderThickness.Left, t.Text, t.TextWrapping, t.TextTrimming, t.MaxHeight);
                    look.TryAdd(l.Text == reason ? "open" : l.Text == v.Words!.KeepAccess ? "clear" : l.Kind.ToString(), seen);
                }
            }
            catch (Exception ex) { failed = ex; }
            finally { (Shell.Bundle, Shell.Ranked, Shell.Findings) = before; Shell.FillConflicts(); }
        });
        Assert.True(failed is null, "the list did not draw: " + failed);
        var open = look["open"];
        Assert.Equal((reason, TextWrapping.Wrap, TextTrimming.None, double.PositiveInfinity), (open.Text, open.Wrap, open.Trim, open.Most));
        Assert.Contains("measured clear", look["clear"].Text);
        foreach (var other in new[] { "clear", "Warning", "Interaction" })
        {
            Assert.NotEqual(look[other].Ink, open.Ink);
            Assert.Equal(0, look[other].Left);
        }
        Assert.True(open.Left > 0 && open.Edge.A > 0, "no bar is drawn beside it");              // not by the colour of the words alone
    }

    [Fact]
    public void The_words_behind_the_count_say_how_many_are_not_settled()
    {
        var v = AccessSaved.SeatsReopened();
        var said = Launcher.ClashCounts([new CheckStatus(AccessRows.NpcCheckId, "ran", null, null)], null, v).AccessWords;
        Assert.Equal(AccessTally.CountWords(v) + " " + v.Words!.NotSettled, said);
        Assert.Contains("could not be settled", said);
    }
}
