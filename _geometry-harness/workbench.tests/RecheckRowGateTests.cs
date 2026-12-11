using Mutagen.Bethesda.Plugins;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>M5 (maintainability finding 5): a re-check's result is shown on the banner only while the row it was run for is
/// still the one shown, by the same open number (<see cref="SceneDirector.Intent"/>). Each case enters through
/// <see cref="WorkbenchHost.StartRecheck"/> (the state tools' re-check, the same <c>RecheckAsync</c> a write runs) on a host
/// with no window and no GL (<see cref="NavCompareOpenTests.Hosted"/>), and opens rows through <see cref="Shell.OpenRow"/>
/// in the shown scene. The real <see cref="Recheck.RunAll"/> runs on a worker thread and refuses at once (the row's check
/// has no probe re-run), so its answer comes back on the UI thread only after the test's own synchronous opens: nothing
/// stands in for the runner, and the success branch is not reached (it needs probes).</summary>
[Collection("Shell"), Trait("tier", "integration")]
public sealed class RecheckRowGateTests
{
    const string OpenCell = "009001:Skyrim.esm";
    const string Check = "geometry.m5-no-probe";
    const string Refused = "re-check refused: a geometry.m5-no-probe row has no probe re-run here.";
    /// <summary>The log line a re-check of row A writes in place of the banner when another open came since it started.</summary>
    const string Overtaken = "The re-check of conflict 1 ended after another open, or a rebuild or close of the scene, so its result is kept for conflict 1's next opening and not put on the banner: " + Refused;
    const System.Reflection.BindingFlags Own = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;

    static RankedRow Row(int rank, string refKey) =>
        new(rank, new ConflictRow("m5|" + refKey, Check, "OVERLAP", "HcWiBase.esm", "HcWiMove.esp", "", refKey, null,
                                  HarnessShared.PhysicalState.Holds, OpenCell, null, null, null, null, "measured", null), true, 0, "", 0, "", 0, "", 0, "");

    static readonly RankedRow A = Row(1, "000999:HcWiBase.esm"), B = Row(2, "000997:HcWiBase.esm");

    /// <summary>Row A opened in the shown scene, a written patch WbM5.esp in the write target's output folder, a bundle; the
    /// re-check of A started; then <paramref name="meanwhile"/> (synchronous, before the re-check's answer can run); the
    /// banner as <paramref name="meanwhile"/> left it, the banner after the re-check ended, its refusal and the log lines it
    /// wrote after <paramref name="meanwhile"/>.</summary>
    static async Task<(string Before, string After, string? Refusal, List<string> Said)> RecheckA(Action meanwhile)
    {
        using var o = new NavCompareOpenTests.NavOrder();
        var root = Path.GetDirectoryName(o.Order.Instance)!;
        var output = Path.Combine(root, "out"); var folder = Path.Combine(output, "SkyWright - WbM5");
        Directory.CreateDirectory(folder); File.WriteAllBytes(Path.Combine(folder, "WbM5.esp"), Array.Empty<byte>());
        var bundle = Path.Combine(root, "bundle"); Directory.CreateDirectory(bundle);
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
                Shell.OpenRow(A);
                var t = h.StartRecheck("WbM5");
                meanwhile();
                var before = Shell.BannerText;
                int from = WorkbenchHost.Log.Count;
                await t;
                return (before, Shell.BannerText, h.RecheckRefusal, WorkbenchHost.Log.Skip(from).ToList());
            }
            finally { Shell.Bundle = bundleBefore; Shell.CurrentRow = rowBefore; WorkbenchHost.ManualTarget = targetBefore; }
        });
    }

    /// <summary>Case 2 (red before M5): A's re-check fails after row B is opened. B's banner stays exactly as B's landing left
    /// it; the failure is A's: kept as the re-check's refusal (the status bar's "re-check refused" and workbench_state's
    /// <c>recheck.refused</c>) and said in the log by A's row.</summary>
    [Fact]
    public async Task M5_2_a_recheck_failing_after_another_row_is_opened_leaves_that_rows_banner()
    {
        var (bannerB, after, refusal, said) = await RecheckA(() => Shell.OpenRow(B));
        Assert.Equal(bannerB, after);
        Assert.Equal("a geometry.m5-no-probe row has no probe re-run here.", refusal);
        Assert.Contains(Overtaken, said);
    }

    /// <summary>Case 4 (control, green before and after M5): no row is opened while A's re-check runs; its refusal is on the banner.</summary>
    [Fact]
    public async Task M5_4_control_a_recheck_ending_on_its_own_row_says_its_result_on_the_banner()
    {
        var (_, after, _, _) = await RecheckA(() => { });
        Assert.Equal(Refused, after);
    }

    /// <summary>Case 5 (red before M5): A, then B, then A again while A's re-check runs. The open number changed, so the
    /// re-check started for the first open of A is not shown over the second: the banner stays as A's second landing left it.</summary>
    [Fact]
    public async Task M5_5_a_recheck_ending_after_its_row_was_opened_again_leaves_the_new_opens_banner()
    {
        var (bannerA2, after, _, said) = await RecheckA(() => { Shell.OpenRow(B); Shell.OpenRow(A); });
        Assert.Equal(bannerA2, after);
        Assert.Contains(Overtaken, said);
    }
}
