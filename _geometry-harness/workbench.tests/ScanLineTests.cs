using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Correction A8: an ended scan's top line ("6% · Stopped after 0 checks of 15 · 0:09") gives way when something
/// else is opened; opening that scan's own results keeps it, and a running scan always keeps its line.</summary>
[Trait("tier", "unit")]
public sealed class ScanLineTests
{
    const string Run = @"C:\hc-runs\s1\workfolder\runs\20261208T090616Z";

    [Fact]
    public void OpeningSomethingElsePutsAwayAnEndedScansLine()
    {
        Assert.True(LauncherView.PutsAwayScanLine(Run, false, @"C:\hc-runs\runcopy\20261208T082530Z\run\bundle"));
        Assert.False(LauncherView.PutsAwayScanLine(Run, false, Run + @"\run\bundle"));          // its own results
        Assert.False(LauncherView.PutsAwayScanLine(Run + @"\", false, Run.ToUpperInvariant()));  // the same folder, any case
        Assert.False(LauncherView.PutsAwayScanLine(Run, true, @"C:\elsewhere"));                // a running scan
        Assert.False(LauncherView.PutsAwayScanLine(null, false, @"C:\elsewhere"));              // no scan
        Assert.True(LauncherView.PutsAwayScanLine(Run, false, Run + "-other"));                 // a sibling folder is not inside
    }
}
