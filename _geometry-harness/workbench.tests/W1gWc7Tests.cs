using System.Windows;
using System.Windows.Controls;
using Workbench;
using Xunit;
using static WorkbenchTests.W1fListAndCountTests;
using static WorkbenchTests.W1gProofTests;

namespace WorkbenchTests;

/// <summary>W1g (WC-7, RW1f-4 (a) and (c)): what W1f changed besides the count, each with its own test and arm, on the
/// stand-in <c>wc7-lab</c> (<see cref="W1gStandIns"/>: w1d-scan read as a lab bundle on its candidate arm, not a manual run,
/// with one switch-on row found in both load orders between Dup.esp, whose winning copy S provides, and Third.esp), read
/// through the app's real reader. Expected rows are written out by hand.</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class W1gWc7Tests
{
    const string DupThird = "row overlap|000800:dup.esp|000800:third.esp";
    const string R1 = F + "000860:dup.esp|000861:third.esp";

    static ListBox ListOf(string field) => (ListBox)typeof(Shell).GetField(field, System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;

    /// <summary>The weight each drawn row or other issue of <paramref name="list"/> is drawn in, by identity.</summary>
    static Dictionary<string, FontWeight> Weights(string list, Action fill)
    {
        var got = new Dictionary<string, FontWeight>();
        ShellCollection.Ui.Value.Invoke(() =>
        {
            fill();
            foreach (var i in ListOf(list).Items.OfType<ListBoxItem>())
                switch (i.Tag)
                {
                    case RankedRow r: got[RowId(r.Row)] = i.FontWeight; break;
                    case RankedFinding f: got[FindingId(f.Row)] = i.FontWeight; break;
                }
        });
        return got;
    }

    /// <summary>WC-7 (b) / RW1f-4 (a): on a lab bundle read on a candidate arm, the object overlap row Dup.esp x Third.esp, found
    /// in both load orders, names Dup.esp, whose winning copy S provides: it stays among the rows read, is counted, and is
    /// drawn once among S's rows, bold, with the box off and on. By hand, N is 5: C.esp x D.esp, S.esp x Dup.esp, S.esp x
    /// Third.esp, Dup.esp x Third.esp and the switch-on row (A.esp x B.esp, in both and naming no plugin of S's, is not).</summary>
    [Fact]
    public void W1g_WC7_a_lab_bundle_draws_a_row_found_in_both_naming_the_mods_winning_plugin_among_its_rows()
    {
        OnScan("standin:wc7-lab", ReportMode.LoadOrder, (_, whole) =>
        {
            Assert.False(whole.Manual);
            var dt = Assert.Single(whole.Rows, r => RowId(r) == DupThird);
            Assert.True(dt.NewOnArm == false && dt.Standing == RowScope.Conflict, $"the fixture: Dup.esp x Third.esp new {dt.NewOnArm}, stands {dt.Standing}");
            var counted = new[] { "row overlap|000800:c.esp|000800:d.esp", "row overlap|000800:dup.esp|000801:s.esp", "row overlap|000800:third.esp|000801:s.esp", DupThird, R1 }.ToHashSet();
            foreach (bool box in new[] { false, true })
            {
                var s = Draw(box, false, false);
                Assert.True(s.N == 5, $"N {s.N}, 5 by hand");
                Assert.True(s.Mine.Count(id => id == DupThird) == 1, $"Dup.esp x Third.esp drawn {s.Mine.Count(id => id == DupThird)} time(s) among S's rows, box {(box ? "on" : "off")}");
                Assert.DoesNotContain(DupThird, s.Others);
                Assert.True(counted.SetEquals(s.Mine), $"drawn {string.Join("; ", s.Mine)}");
                var w = Weights("ConflictList", () => { Shell.ShowAll = box; Shell.FillConflicts(); });
                Assert.Equal(FontWeights.SemiBold, w[DupThird]);
            }
        });
    }

    /// <summary>WC-7 (c) / RW1f-4 (b): the switch-on row Dup.esp x Third.esp, found in both load orders, names only Dup.esp of
    /// S's: it is the mod's (ranked with S's rows) and drawn bold on the Other issues tab. On In the world no other issue's
    /// line is drawn bold, this one's included (Shell.FillConflicts' "finding" lines, unchanged by W1f), so the "both tabs"
    /// of WC-7's words holds for the ranking on both and for bold on the Other issues tab.</summary>
    [Fact]
    public void W1g_WC7_c_an_other_issue_found_in_both_naming_the_mods_winning_plugin_is_bold_on_the_other_issues_tab()
    {
        OnScan("standin:wc7-lab", ReportMode.LoadOrder, (_, whole) =>
        {
            var f = Assert.Single(whole.Findings, x => FindingId(x) == R1);
            Assert.True(f.NewOnArm == false && f.Standing == RowScope.Conflict, $"the fixture: new {f.NewOnArm}, stands {f.Standing}");
            var ranked = Assert.Single(Shell.Findings, x => FindingId(x.Row) == R1);
            Assert.True(ranked.InvolvesTarget, "the switch-on row naming Dup.esp is not ranked as S's");
            Assert.Equal(FontWeights.SemiBold, Weights("FindingList", Shell.FillFindings)[R1]);
            var world = Weights("ConflictList", () => { Shell.ShowAll = false; Shell.ShowFindingsOnly = false; Shell.FillConflicts(); });
            Assert.Equal(FontWeights.Normal, world[R1]);
        });
    }
}
