using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>M5c (review M5): what a re-check that ends while its row is not the one shown still says, and where. Each case
/// enters through <see cref="WorkbenchHost.StartRecheck"/> (the state tools' re-check, the same <c>RecheckAsync</c> a write
/// runs) on a host with no window and no GL (<see cref="NavCompareOpenTests.Hosted"/>), and opens rows through
/// <see cref="Shell.OpenRow"/> in the shown scene, as <see cref="RecheckRowGateResolvedTests"/> does. Only the probe run
/// stands in: <see cref="WorkbenchHost.RecheckRun"/> waits until the test releases it and then answers "resolved" for row A.</summary>
[Collection("Shell"), Trait("tier", "integration")]
public sealed class RecheckOffScreenTests
{
    const string OpenCell = "009001:Skyrim.esm";
    const string RowA = "m5|000999:HcWiBase.esm";
    const System.Reflection.BindingFlags Own = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    static RankedRow Row(int rank, string refKey) =>
        new(rank, new ConflictRow("m5|" + refKey, "geometry.m5-no-probe", "OVERLAP", "HcWiBase.esm", "HcWiMove.esp", "", refKey, null,
                                  HarnessShared.PhysicalState.Holds, OpenCell, null, null, null, null, "measured", null), true, 0, "", 0, "", 0, "", 0, "");

    static readonly RankedRow A = Row(1, "000999:HcWiBase.esm"), B = Row(2, "000997:HcWiBase.esm");

    /// <summary>Row A opened, its re-check started with the held run; <paramref name="meanwhile"/> while the run is held; then
    /// the run released with "resolved" and the re-check awaited. Returns the status bar's first line after it ended.</summary>
    static async Task<string> StatusAfterRecheckOfA(Action meanwhile)
    {
        using var o = new NavCompareOpenTests.NavOrder();
        var root = Path.GetDirectoryName(o.Order.Instance)!;
        var output = Path.Combine(root, "out"); var folder = Path.Combine(output, "SkyWright - WbM5");
        Directory.CreateDirectory(folder); File.WriteAllBytes(Path.Combine(folder, "WbM5.esp"), Array.Empty<byte>());
        var bundle = Path.Combine(root, "bundle"); Directory.CreateDirectory(bundle);
        var answer = new RecheckResult(new RowVerdict(RowA, "resolved", "vanished", "the overlap is gone."), Array.Empty<RowVerdict>(),
                                       "m5c held run", Array.Empty<string>(), "the held run has no build.", 1.0);
        using var release = new ManualResetEventSlim();
        return await NavCompareOpenTests.OnUi(async () =>
        {
            var (bundleBefore, rowBefore, targetBefore) = (Shell.Bundle, Shell.CurrentRow, WorkbenchHost.ManualTarget);
            try
            {
                Shell.BundleOrder = o.Order;
                Shell.Bundle = new BundleConflicts { Dir = bundle, PlanId = "p", Arm = "candidate-01", Targets = ["HcWiMove.esp"], VerifyPath = "", VerifySummary = "",
                    Rows = [], Notes = [], EmitsRead = [], Checks = [] };
                WorkbenchHost.ManualTarget = new WriteTarget(o.Order.Instance, o.Order.Profile, Path.Combine(o.Order.Game, "Data"), output);
                SceneDirector.Began(o.Order, new SceneRequest(o.Order, OpenCell, null, "shown", ReadOnly: false), Array.Empty<string>());
                var h = NavCompareOpenTests.Hosted(); Shell.Current = h;
                ((InteractiveOptions)typeof(WorkbenchHost).GetField("_opt", Own)!.GetValue(h)!).PickShapes = new();
                typeof(WorkbenchHost).GetField("_status", Own)!.SetValue(h, new System.Windows.Controls.TextBlock());
                typeof(WorkbenchHost).GetField("_outDir", Own)!.SetValue(h, Path.Combine(root, "wb-out"));
                h.RecheckRun = (_, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _, _) =>
                {
                    if (!release.Wait(TimeSpan.FromMinutes(1))) throw new TimeoutException("the test never released the held re-check run.");
                    return answer;
                };
                Shell.OpenRow(A);
                var t = h.StartRecheck("WbM5");
                meanwhile();
                release.Set();
                await t;
                return h.StatusText.Split('\n')[0];
            }
            finally { release.Set(); Shell.Bundle = bundleBefore; Shell.CurrentRow = rowBefore; WorkbenchHost.ManualTarget = targetBefore; }
        });
    }

    /// <summary>M5c-2 (RM5-1, red before): A's re-check ends resolved while row B is shown. The status bar's re-check words
    /// are not gated; they name the row they are about as the list numbers it, so B's status bar does not read as B's.</summary>
    [Fact]
    public async Task M5c_2_the_status_bars_recheck_words_name_the_row_they_are_about()
    {
        var status = await StatusAfterRecheckOfA(() => Shell.OpenRow(B));
        Assert.EndsWith("  |  last re-check (conflict 1): resolved, 0 new", status);
    }
}
