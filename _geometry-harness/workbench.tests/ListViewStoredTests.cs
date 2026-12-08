using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Last corrections, 34 point 5: the Start page asks for the held counts every second (<c>Launcher.Clashes</c>
/// through <c>Shell.HeldNow</c>). The list is built when it changes and the asks read it; it is built again only when what
/// it was built from changes: the rows, a switch, or the decisions file. The rows are the real Sewers ones
/// (<see cref="ClashMergeTests"/>' fixture), so the stored counts are the ones the list holds.</summary>
[Collection("Shell")]
public sealed class ListViewStoredTests
{
    [Fact]
    public void The_list_is_built_once_until_its_rows_a_switch_or_a_decision_change()
    {
        var (_, _, rows, all) = ClashMergeTests.Read();
        var before = (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly);
        string? workBefore = Environment.GetEnvironmentVariable("WB_WORK");
        string work = Path.Combine(Path.GetTempPath(), "sw-view-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        Environment.SetEnvironmentVariable("WB_WORK", work);
        try
        {
            Shell.Bundle = new BundleConflicts { Dir = work, PlanId = "stand-in", Arm = "candidate-01", Targets = [], VerifyPath = "", VerifySummary = "",
                Rows = [], Notes = [], EmitsRead = [] };
            Shell.Ranked = rows; Shell.Findings = all;
            Shell.ShowAll = true; Shell.ShowDecided = false; Shell.ShowFindingsOnly = true;
            string decisions = Path.Combine(new LiveSurface().WorkFolder!, DecisionStore.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(decisions)!);
            if (File.Exists(decisions)) File.Delete(decisions);

            var first = Shell.ViewNow();
            Assert.NotNull(first);
            Assert.Equal(13, first!.Held.Values.Sum());                    // the list's own figure: 13 switch-on rows held
            Assert.Same(first, Shell.ViewNow());                           // the next ask (a timer tick) builds nothing
            Assert.Equal(13, Shell.HeldNow().Values.Sum());

            Shell.ShowDecided = true;                                      // a switch: built again
            var switched = Shell.ViewNow();
            Assert.NotSame(first, switched);
            Assert.Same(switched, Shell.ViewNow());

            Shell.Ranked = rows.ToList();                                  // rows loaded again: built again
            var reloaded = Shell.ViewNow();
            Assert.NotSame(switched, reloaded);

            File.WriteAllText(decisions, "[]");                            // a decision made (the file changed): built again
            var decided = Shell.ViewNow();
            Assert.NotSame(reloaded, decided);
            Assert.Same(decided, Shell.ViewNow());
            File.SetLastWriteTimeUtc(decisions, DateTime.UtcNow.AddMinutes(1));
            Assert.NotSame(decided, Shell.ViewNow());

            Shell.Bundle = null;                                           // nothing open: nothing listed
            Assert.Null(Shell.ViewNow());
            Assert.Empty(Shell.HeldNow());
        }
        finally
        {
            (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly) = before;
            Environment.SetEnvironmentVariable("WB_WORK", workBefore);
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }
}
