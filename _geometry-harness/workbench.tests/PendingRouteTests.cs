using System.Numerics;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>A blocked-path row's route is drawn only by the landing it was opened for (item 29, correction 4): a refused
/// open clears it, and opening any other row replaces it, so a later landing never draws an old route on another object.</summary>
[Collection("Shell")]
public sealed class PendingRouteTests
{
    static readonly IReadOnlyList<Vector3> Route = new[] { new Vector3(0, 0, 0), new Vector3(64, 0, 0) };

    [Fact]
    public void A_refused_open_leaves_no_route_behind()
    {
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var order = Shell.BundleOrder; var current = Shell.Current;
            try
            {
                Shell.BundleOrder = null;                                    // no scene and no results order: the open is refused
                Shell.OpenRef("000802:Syn.esp", "000901:Syn.esp", Route);
                Assert.Null(Shell.PendingRoute);
            }
            finally { Shell.BundleOrder = order; Shell.PendingRoute = null; }
        });
    }

    [Fact]
    public void Opening_a_row_without_a_route_replaces_an_earlier_route()
    {
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                Shell.PendingRoute = ("000802:Syn.esp", Route, null);               // an earlier blocked-path open still waiting
                Shell.OpenRef("000777:Syn.esp", null);                        // a clash row: it carries no route
                Assert.Null(Shell.PendingRoute);
            }
            finally { Shell.PendingRoute = null; }
        });
    }
}
